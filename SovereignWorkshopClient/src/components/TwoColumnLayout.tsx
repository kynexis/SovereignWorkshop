import React from 'react'

type Props = {
    left: React.ReactNode
    right: React.ReactNode
}

export const TwoColumnLayout: React.FC<Props> = ({ left, right }) => {
    return (
        <div className="two-col-root">
            <div className="left-col">{left}</div>
            <div className="splitter" />
            <div className="right-col">{right}</div>
        </div>
    )
}